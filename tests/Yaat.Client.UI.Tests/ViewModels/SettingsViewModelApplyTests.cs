using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim.Situation;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Apply commits the Settings window's edits without closing it, as often as the user presses it: each commit
/// raises <see cref="SettingsViewModel.Applied"/>, an edit made after it stays out of the preferences until the
/// next one, and a commit writes a window's always-on-top setting only when it changed since the last one.
/// </summary>
public class SettingsViewModelApplyTests
{
    [AvaloniaFact(Timeout = 60_000)]
    public void ApplyThenALaterEdit_KeepsTheAppliedValue_AndLeavesTheLaterEditUncommitted()
    {
        int original = new UserPreferences().TerminalFontSize;
        var vm = new SettingsViewModel();
        int applied = 0;
        vm.Applied += () => applied++;

        vm.TerminalFontSize = original + 2;
        vm.ApplyCommand.Execute(null);
        vm.TerminalFontSize = original + 4;

        Assert.Equal(1, applied);
        Assert.Equal(original + 2, new UserPreferences().TerminalFontSize);

        vm.ApplyCommand.Execute(null);

        Assert.Equal(2, applied);
        Assert.Equal(original + 4, new UserPreferences().TerminalFontSize);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_PersistsBothSoloPacingDefaults()
    {
        var vm = new SettingsViewModel { SoloParkingInitialCallupIntervalSeconds = 40, SoloArrivalGeneratorRatePercent = 35 };
        vm.ApplyCommand.Execute(null);

        var stored = new UserPreferences();
        Assert.Equal(50, stored.SoloParkingInitialCallupRatePercent);
        Assert.Equal(35, stored.SoloArrivalGeneratorRatePercent);
        Assert.Equal("Once per 40 sec", vm.SoloParkingInitialCallupIntervalLabel);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_PersistsTheScenarioBackupCount()
    {
        var vm = new SettingsViewModel();
        Assert.Equal(new UserPreferences().ScenarioBackupsKept, vm.ScenarioBackupsKept);

        vm.ScenarioBackupsKept = 25;
        vm.ApplyCommand.Execute(null);

        Assert.Equal(25, new UserPreferences().ScenarioBackupsKept);
    }

    /// <summary>
    /// A stored call-up rate the interval slider cannot show exactly (150% sits between 10 s and 20 s) survives an Apply
    /// that did not touch the slider, instead of snapping to the slider's nearest value.
    /// </summary>
    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_LeavesAnUntouchedOffGridPacingDefaultAsStored()
    {
        new UserPreferences().SetSoloPacingRates(150, 35);
        var vm = new SettingsViewModel();

        vm.ApplyCommand.Execute(null);

        var stored = new UserPreferences();
        Assert.Equal(150, stored.SoloParkingInitialCallupRatePercent);
        Assert.Equal(35, stored.SoloArrivalGeneratorRatePercent);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_FlagsAnLlmPathChange()
    {
        var vm = new SettingsViewModel();

        vm.LlmModelPath += ".other.gguf";
        vm.ApplyCommand.Execute(null);

        Assert.True(vm.LastApplyChangedSpeechModels);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_FlagsAnLlmGpuLayersChange()
    {
        var vm = new SettingsViewModel();

        vm.LlmGpuLayers += 1;
        vm.ApplyCommand.Execute(null);

        Assert.True(vm.LastApplyChangedSpeechModels);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_FlagsAWhisperSizeChangeOnlyWhileWhisperIsTheEngine()
    {
        SaveSttEngine(SttEngine.RasrV2Fp32);
        var rasr = new SettingsViewModel();

        rasr.WhisperModelSize += "-other";
        rasr.ApplyCommand.Execute(null);

        Assert.False(rasr.LastApplyChangedSpeechModels);

        SaveSttEngine(SttEngine.Whisper);
        var whisper = new SettingsViewModel();

        whisper.WhisperModelSize += "-other";
        whisper.ApplyCommand.Execute(null);

        Assert.True(whisper.LastApplyChangedSpeechModels);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_WithNoSpeechChange_FlagsNothing()
    {
        var vm = new SettingsViewModel();

        vm.ApplyCommand.Execute(null);
        Assert.False(vm.LastApplyChangedSpeechModels);

        vm.LlmGpuLayers += 1;
        vm.ApplyCommand.Execute(null);
        vm.ApplyCommand.Execute(null);

        Assert.False(vm.LastApplyChangedSpeechModels);
    }

    private static void SaveSttEngine(SttEngine engine)
    {
        var preferences = new UserPreferences();
        preferences.SetSpeechSettings(
            preferences.SpeechEnabled,
            preferences.WhisperModelSize,
            preferences.LlmModelPath,
            preferences.LlmGpuLayers,
            preferences.AutoFocusInputAfterSpeech,
            engine,
            preferences.SttMode,
            preferences.SttDevice
        );
    }

    // The text names each of these, in this order.
    private static void AssertNames(string? text, params string[] names)
    {
        Assert.NotNull(text);
        int from = 0;
        foreach (string name in names)
        {
            int at = text.IndexOf(name, from, StringComparison.Ordinal);
            Assert.True(at >= 0, $"\"{text}\" does not name {name} after character {from}");
            from = at + name.Length;
        }
    }

    private static KeybindRow Row(SettingsViewModel vm, string id) => vm.KeybindRows.Single(r => r.Id == id);

    private static void Capture(SettingsViewModel vm, string id, Key key, KeyModifiers modifiers)
    {
        Row(vm, id).StartCaptureCommand.Execute(null);
        vm.CaptureKey(key, modifiers);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void AClashBetweenTwoRows_BlocksApply_AndNamesTheOtherActionOnBoth()
    {
        var vm = new SettingsViewModel();
        int applied = 0;
        vm.Applied += () => applied++;

        Capture(vm, "TakeControl", Key.L, KeyModifiers.Control | KeyModifiers.Shift);

        // The combo is accepted into the row, so the user sees what they pressed.
        Assert.Equal("Ctrl+Shift+L", Row(vm, "TakeControl").Combo);
        Assert.True(vm.HasKeybindClash);
        Assert.EndsWith(Row(vm, "PopOutAircraftList").Name, Row(vm, "TakeControl").ClashMessage, StringComparison.Ordinal);
        Assert.EndsWith(Row(vm, "TakeControl").Name, Row(vm, "PopOutAircraftList").ClashMessage, StringComparison.Ordinal);
        AssertNames(vm.KeybindClashSummary, Row(vm, "TakeControl").Name, Row(vm, "PopOutAircraftList").Name, "Keys");
        Assert.Null(Row(vm, "QuickBookmark").ClashMessage);
        Assert.False(vm.CanApply);
        Assert.False(vm.ApplyCommand.CanExecute(null));
        Assert.Equal(vm.KeybindClashSummary, vm.ApplyBlockedSummary);
        Assert.Equal(0, applied);
    }

    /// <summary>A key clash and an invalid quick command block Apply together, the summary names both, and Apply returns once both clear.</summary>
    [AvaloniaFact(Timeout = 60_000)]
    public void AClashAndAQuickCommandError_BothBlockApply_AndTheSummaryNamesBoth()
    {
        var vm = new SettingsViewModel();
        int canExecuteChanges = 0;
        vm.ApplyCommand.CanExecuteChanged += (_, _) => canExecuteChanges++;

        Capture(vm, "TakeControl", Key.L, KeyModifiers.Control | KeyModifiers.Shift);
        vm.SelectedQuickCommandSituation = vm.QuickCommandSituations.Single(r => r.Situation == AircraftSituation.Taxiing);
        vm.AddQuickCommandCustomEntry();

        Assert.False(vm.CanApply);
        Assert.False(vm.ApplyCommand.CanExecute(null));
        string situation = vm.SelectedQuickCommandSituation.Name;
        string[] reasons = vm.ApplyBlockedSummary!.Split('\n');
        Assert.Equal(2, reasons.Length);
        Assert.Equal(vm.KeybindClashSummary, reasons[0]);
        AssertNames(reasons[1], situation, "Quick commands");

        Capture(vm, "TakeControl", Key.Y, KeyModifiers.Control);
        Assert.False(vm.ApplyCommand.CanExecute(null));
        Assert.Equal(reasons[1], vm.ApplyBlockedSummary);

        QuickCommandEntryRow row = vm.QuickCommandEntries[^1];
        row.Label = "West";
        row.CommandText = "FH 270";

        Assert.True(vm.CanApply);
        Assert.True(vm.ApplyCommand.CanExecute(null));
        Assert.Null(vm.ApplyBlockedSummary);
        Assert.True(canExecuteChanges >= 4, $"Apply's CanExecute should change with each blocking input; it changed {canExecuteChanges} times.");
    }

    [AvaloniaTheory(Timeout = 60_000)]
    [InlineData(Key.M, "Also used by Measure tool", "Also used by Measure tool")]
    [InlineData(Key.F, "Also used by Strips and vTDLS find, Notes find", "Also used by Strips and vTDLS find")]
    [InlineData(Key.D, "Also used by Ground view debug overlay", "Also used by Ground view debug overlay")]
    public void AClashWithAFixedChord_BlocksApply_AndNamesTheFixedAction(Key key, string message, string macMessage)
    {
        var vm = new SettingsViewModel();

        Capture(vm, "QuickBookmark", key, KeyModifiers.Control);

        Assert.True(vm.HasKeybindClash);
        Assert.Equal(OperatingSystem.IsMacOS() ? macMessage : message, Row(vm, "QuickBookmark").ClashMessage);
    }

    /// <summary>A keybind on a Radar key-table key (an action row, a word row, a hold row) clashes with that Radar key.</summary>
    [AvaloniaTheory(Timeout = 60_000)]
    [InlineData(Key.F2, KeyModifiers.Control, "Also used by Radar STARS MAPS", true)]
    [InlineData(Key.F3, KeyModifiers.None, "Also used by Radar STARS INIT, Radar ERAM QT", false)]
    [InlineData(Key.F1, KeyModifiers.None, "Also used by Radar ERAM QF, Radar STARS beacon readout", false)]
    public void AKeybindOnARadarTableKey_IsAClash(Key key, KeyModifiers modifiers, string message, bool controlRow)
    {
        var vm = new SettingsViewModel();

        Capture(vm, "PopOutRadarView", key, modifiers);

        // On macOS the Radar's Control rows are Cmd chords, which Settings cannot capture, so they are not listed there.
        bool listed = !controlRow || !OperatingSystem.IsMacOS();
        Assert.Equal(listed, vm.HasKeybindClash);
        Assert.Equal(listed ? message : null, Row(vm, "PopOutRadarView").ClashMessage);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void CtrlH_ClashesWithNotesReplace_OffMacOSOnly()
    {
        var vm = new SettingsViewModel();

        Capture(vm, "QuickBookmark", Key.H, KeyModifiers.Control);

        if (OperatingSystem.IsMacOS())
        {
            Assert.False(vm.HasKeybindClash);
        }
        else
        {
            Assert.True(vm.HasKeybindClash);
            Assert.Equal("Also used by Notes replace", Row(vm, "QuickBookmark").ClashMessage);
        }
    }

    /// <summary>The window's OK and Apply handlers call Execute directly, so Apply itself refuses while a quick command is invalid.</summary>
    [AvaloniaFact(Timeout = 60_000)]
    public void ExecutingApply_WithAQuickCommandError_PersistsNothing()
    {
        int original = new UserPreferences().TerminalFontSize;
        var vm = new SettingsViewModel();
        int applied = 0;
        vm.Applied += () => applied++;
        vm.TerminalFontSize = original + 2;
        vm.SelectedQuickCommandSituation = vm.QuickCommandSituations.Single(r => r.Situation == AircraftSituation.Taxiing);
        vm.AddQuickCommandCustomEntry();
        Assert.False(vm.CanApply);

        vm.ApplyCommand.Execute(null);

        var stored = new UserPreferences();
        Assert.Equal(original, stored.TerminalFontSize);
        Assert.Empty(stored.QuickCommandOverrides);
        Assert.Equal(0, applied);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ResolvingTheClash_ReEnablesApply_AndClearsBothMessages()
    {
        var vm = new SettingsViewModel();
        Capture(vm, "TakeControl", Key.L, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.True(vm.HasKeybindClash);

        Capture(vm, "TakeControl", Key.Y, KeyModifiers.Control);

        Assert.False(vm.HasKeybindClash);
        Assert.Null(Row(vm, "TakeControl").ClashMessage);
        Assert.Null(Row(vm, "PopOutAircraftList").ClashMessage);
        Assert.True(vm.CanApply);
        Assert.True(vm.ApplyCommand.CanExecute(null));
        Assert.Null(vm.ApplyBlockedSummary);

        vm.ApplyCommand.Execute(null);

        Assert.Equal("Ctrl+Y", new UserPreferences().TakeControlKey);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ABareLetter_IsRefusedForAWindowHotkey_ButAFunctionKeyIsAccepted()
    {
        var vm = new SettingsViewModel();
        string before = Row(vm, "PopOutRadarView").Combo;

        Capture(vm, "PopOutRadarView", Key.K, KeyModifiers.None);

        Assert.Equal(before, Row(vm, "PopOutRadarView").Combo);
        Assert.Equal("Add Ctrl or Alt, or use F12 or above", Row(vm, "PopOutRadarView").CaptureHint);
        // Still listening, so the next press can carry the modifier.
        Assert.True(vm.IsCapturingKey);

        vm.CaptureKey(Key.F6, KeyModifiers.None);

        Assert.Equal("F6", Row(vm, "PopOutRadarView").Combo);
        Assert.Null(Row(vm, "PopOutRadarView").CaptureHint);
        Assert.False(vm.IsCapturingKey);

        // A bare Escape cannot be a window hotkey, so it backs out of the capture and keeps the combo.
        Capture(vm, "PopOutRadarView", Key.Escape, KeyModifiers.None);

        Assert.False(vm.IsCapturingKey);
        Assert.Equal("F6", Row(vm, "PopOutRadarView").Combo);
        Assert.Equal("F6", Row(vm, "PopOutRadarView").Display);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void FocusCommandInput_AcceptsABareKey()
    {
        var vm = new SettingsViewModel();

        Capture(vm, "FocusInput", Key.F, KeyModifiers.None);

        Assert.Equal("F", Row(vm, "FocusInput").Combo);
        Assert.False(vm.IsCapturingKey);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void APushToTalkClash_ShowsOnThePttRow_AndNamesTheSpeechSection()
    {
        var vm = new SettingsViewModel();

        vm.StartPttKeyCaptureCommand.Execute(null);
        vm.CaptureKey(Key.T, KeyModifiers.Control);

        Assert.True(vm.HasKeybindClash);
        Assert.EndsWith(Row(vm, "TakeControl").Name, vm.PttKeyClashMessage, StringComparison.Ordinal);
        AssertNames(vm.KeybindClashSummary, Row(vm, "TakeControl").Name, "Keys", Row(vm, "Ptt").Name, "Speech");
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_WritesEveryKeybind_AndANewPreferencesReadsThemBack()
    {
        var vm = new SettingsViewModel();
        Key[] functionKeys = [Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6, Key.F7, Key.F9, Key.F10, Key.F11, Key.F12, Key.F13, Key.F14, Key.F15];
        Assert.Equal(functionKeys.Length, vm.KeybindRows.Count);
        foreach ((KeybindRow row, Key key) in vm.KeybindRows.Zip(functionKeys))
        {
            Capture(vm, row.Id, key, KeyModifiers.Control | KeyModifiers.Alt);
        }
        Assert.False(vm.HasKeybindClash);

        vm.ApplyCommand.Execute(null);

        var stored = new UserPreferences();
        string[] expected = [.. functionKeys.Select(k => $"Ctrl+Alt+{k}")];
        string[] actual =
        [
            stored.AircraftSelectKey,
            stored.FocusInputKey,
            stored.TakeControlKey,
            stored.QuickBookmarkKey,
            stored.PopOutAircraftListKey,
            stored.PopOutGroundViewKey,
            stored.PopOutRadarViewKey,
            stored.PopOutTerminalKey,
            stored.PopOutControllersKey,
            stored.PopOutMetarKey,
            stored.FavoritesBarKey,
            stored.OpenSettingsKey,
            stored.DialectKey,
            stored.PttKey,
        ];
        Assert.Equal(expected, actual);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_WritesEveryQuickCommandList_AndANewPreferencesReadsThemBack()
    {
        var vm = new SettingsViewModel();
        foreach (QuickCommandSituationRow situation in vm.QuickCommandSituations)
        {
            vm.SelectedQuickCommandSituation = situation;
            vm.AddQuickCommandCustomEntry();
            vm.QuickCommandEntries[^1].Label = $"Heading for {situation.Name}";
            vm.QuickCommandEntries[^1].CommandText = "FH 270";
        }
        Assert.False(vm.HasQuickCommandErrors);

        vm.ApplyCommand.Execute(null);

        var stored = new UserPreferences();
        Assert.All(
            vm.QuickCommandSituations,
            situation =>
                Assert.Equal(
                    new CustomQuickCommandEntry($"Heading for {situation.Name}", "FH 270", null, MenuFlightRules.Both),
                    stored.GetQuickCommandList(situation.Situation)[^1]
                )
        );
        Assert.Equal(vm.QuickCommandSituations.Count, stored.QuickCommandOverrides.Count);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ABareLetter_IsAcceptedForPushToTalk()
    {
        var vm = new SettingsViewModel();

        vm.StartPttKeyCaptureCommand.Execute(null);
        vm.CaptureKey(Key.K, KeyModifiers.None);

        Assert.Equal("K", Row(vm, "Ptt").Combo);
        Assert.Equal("K", vm.PttKeyDisplay);
        Assert.False(vm.IsCapturingKey);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void TheDialectRow_FollowsThePendingFocusKey_UntilTheUserSetsIt_AndTakesABareKey()
    {
        var vm = new SettingsViewModel();
        ResetKeys(vm);
        Assert.Equal("Ctrl+OemTilde", Row(vm, "RadarDialect").Combo);

        Capture(vm, "FocusInput", Key.K, KeyModifiers.Control);
        Assert.Equal("OemTilde", Row(vm, "RadarDialect").Combo);
        Assert.False(vm.HasKeybindClash);

        Capture(vm, "RadarDialect", Key.D, KeyModifiers.Alt);
        Assert.Equal("Alt+D", Row(vm, "RadarDialect").Combo);
        Assert.False(vm.IsCapturingKey);

        Capture(vm, "FocusInput", Key.OemTilde, KeyModifiers.None);
        Assert.Equal("Alt+D", Row(vm, "RadarDialect").Combo);

        ResetKeys(vm);
        Assert.Equal("Ctrl+OemTilde", Row(vm, "RadarDialect").Combo);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_LeavesAnUntouchedDialectKeyUnset_SoItKeepsFollowingTheFocusKey()
    {
        var vm = new SettingsViewModel();
        ResetKeys(vm);
        Capture(vm, "FocusInput", Key.K, KeyModifiers.Control);

        vm.ApplyCommand.Execute(null);

        var stored = new UserPreferences();
        Assert.Equal("", stored.DialectKeySetting);
        Assert.Equal("OemTilde", stored.DialectKey);

        ResetKeys(vm);
        vm.ApplyCommand.Execute(null);
        Assert.Equal("Ctrl+OemTilde", new UserPreferences().DialectKey);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void BindingAnotherActionToTheDialectKey_IsAClash()
    {
        var vm = new SettingsViewModel();
        ResetKeys(vm);

        Capture(vm, "TakeControl", Key.OemTilde, KeyModifiers.Control);

        Assert.True(vm.HasKeybindClash);
        Assert.EndsWith(Row(vm, "TakeControl").Name, Row(vm, "RadarDialect").ClashMessage, StringComparison.Ordinal);
        Assert.EndsWith(Row(vm, "RadarDialect").Name, Row(vm, "TakeControl").ClashMessage, StringComparison.Ordinal);
    }

    [AvaloniaTheory(Timeout = 60_000)]
    [InlineData(Key.D, KeyModifiers.None)]
    [InlineData(Key.D, KeyModifiers.Shift)]
    [InlineData(Key.D5, KeyModifiers.None)]
    [InlineData(Key.NumPad5, KeyModifiers.None)]
    [InlineData(Key.Space, KeyModifiers.None)]
    [InlineData(Key.Enter, KeyModifiers.None)]
    [InlineData(Key.Back, KeyModifiers.Shift)]
    [InlineData(Key.Tab, KeyModifiers.None)]
    [InlineData(Key.OemComma, KeyModifiers.None)]
    [InlineData(Key.OemQuestion, KeyModifiers.Shift)]
    [InlineData(Key.OemTilde, KeyModifiers.Shift)]
    public void TheDialectCapture_RefusesAKeyThatTypesText(Key key, KeyModifiers modifiers)
    {
        var vm = new SettingsViewModel();
        ResetKeys(vm);

        Capture(vm, "RadarDialect", key, modifiers);

        Assert.True(vm.IsCapturingKey);
        Assert.Equal(SettingsViewModel.NeedsModifierHint, Row(vm, "RadarDialect").CaptureHint);
        vm.CancelKeyCapture();
        Assert.Equal("Ctrl+OemTilde", Row(vm, "RadarDialect").Combo);
    }

    [AvaloniaTheory(Timeout = 60_000)]
    [InlineData(Key.OemTilde, KeyModifiers.None)]
    [InlineData(Key.D, KeyModifiers.Alt)]
    [InlineData(Key.D, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.F6, KeyModifiers.None)]
    public void TheDialectCapture_TakesTheBacktickAChordOrAnFKey(Key key, KeyModifiers modifiers)
    {
        var vm = new SettingsViewModel();
        ResetKeys(vm);

        Capture(vm, "RadarDialect", key, modifiers);

        // Compared as parsed chords: the backtick's key name can read OemTilde or Oem3, the same key.
        Assert.False(vm.IsCapturingKey);
        Assert.True(KeybindHelper.ParseKeybind(Row(vm, "RadarDialect").Combo, out Key captured, out KeyModifiers capturedModifiers));
        Assert.Equal((key, modifiers), (captured, capturedModifiers));
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ABareEscape_CancelsTheDialectCapture()
    {
        var vm = new SettingsViewModel();
        ResetKeys(vm);

        Capture(vm, "RadarDialect", Key.Escape, KeyModifiers.None);

        Assert.False(vm.IsCapturingKey);
        Assert.Equal("Ctrl+OemTilde", Row(vm, "RadarDialect").Combo);
    }

    [AvaloniaTheory(Timeout = 60_000)]
    [InlineData(Key.T, KeyModifiers.Control | KeyModifiers.Shift, "Radar top-down mode")]
    [InlineData(Key.R, KeyModifiers.Control, "Radar recall")]
    public void TheDialectKeyOnARadarChord_IsAClash(Key key, KeyModifiers modifiers, string radarKey)
    {
        var vm = new SettingsViewModel();
        ResetKeys(vm);

        Capture(vm, "RadarDialect", key, modifiers);

        // On macOS the Radar's chords are Cmd chords, which Settings cannot capture, so they are not listed there.
        bool listed = !OperatingSystem.IsMacOS();
        Assert.Equal(listed, vm.HasKeybindClash);
        Assert.Equal(listed ? $"Also used by {radarKey}" : null, Row(vm, "RadarDialect").ClashMessage);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void TheDialectDefault_StepsAsideForExactlyTheOtherKeybindRows()
    {
        var preferences = new UserPreferences();
        KeybindDescriptor[] others = [.. SettingsViewModel.KeybindDescriptors.Where(d => d.Id != "RadarDialect")];
        string[] written = [.. others.Select((_, i) => $"Ctrl+Alt+F{i + 1}")];
        try
        {
            foreach ((KeybindDescriptor descriptor, string combo) in others.Zip(written))
            {
                descriptor.Write(preferences, combo);
            }

            Assert.Equal(written.Order(StringComparer.Ordinal), preferences.DialectKeyOthers.Order(StringComparer.Ordinal));
        }
        finally
        {
            var defaults = UserPreferences.CreateDefaults();
            foreach (KeybindDescriptor descriptor in others)
            {
                descriptor.Write(preferences, descriptor.Read(defaults));
            }
        }
    }

    private static void ResetKeys(SettingsViewModel vm)
    {
        vm.SelectedSection = SettingsSectionId.Keys;
        vm.ResetSectionCommand.Execute(null);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ResettingTheKeysSection_RestoresEveryRowToItsDefault()
    {
        var vm = new SettingsViewModel();
        var expected = new Dictionary<string, string>
        {
            ["AircraftSelect"] = "Add",
            ["FocusInput"] = "OemTilde",
            ["TakeControl"] = "Ctrl+T",
            ["QuickBookmark"] = "Ctrl+B",
            ["PopOutAircraftList"] = "Ctrl+Shift+L",
            ["PopOutGroundView"] = "Ctrl+Shift+G",
            ["PopOutRadarView"] = "Ctrl+Shift+R",
            ["PopOutTerminal"] = "Ctrl+Shift+E",
            ["PopOutControllers"] = "Ctrl+Shift+C",
            ["PopOutMetar"] = "Ctrl+Shift+M",
            ["FavoritesBar"] = "Ctrl+Shift+F",
            ["OpenSettings"] = "Ctrl+OemComma",
            ["RadarDialect"] = "Ctrl+OemTilde",
        };
        Assert.Equal(expected.Keys, vm.KeysSectionKeybindRows.Select(r => r.Id));

        Key[] functionKeys = [Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6, Key.F7, Key.F9, Key.F10, Key.F11, Key.F12, Key.F13, Key.F14];
        foreach ((KeybindRow row, Key key) in vm.KeysSectionKeybindRows.Zip(functionKeys))
        {
            Capture(vm, row.Id, key, KeyModifiers.Alt);
        }
        Assert.All(vm.KeysSectionKeybindRows, r => Assert.NotEqual(expected[r.Id], r.Combo));

        vm.SelectedSection = SettingsSectionId.Keys;
        vm.ResetSectionCommand.Execute(null);

        Assert.All(vm.KeysSectionKeybindRows, r => Assert.Equal(expected[r.Id], r.Combo));
        Assert.All(vm.KeysSectionKeybindRows, r => Assert.Equal(SettingsViewModel.KeyComboToDisplay(expected[r.Id]), r.Display));
        Assert.False(vm.HasKeybindClash);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_WritesOnlyTheAlwaysOnTopSettingsThatChanged()
    {
        var preferences = new UserPreferences();
        var fired = new List<(string Window, bool IsTopmost)>();
        preferences.WindowTopmostChanged += (window, isTopmost) => fired.Add((window, isTopmost));
        var vm = new SettingsViewModel(preferences);

        vm.ApplyCommand.Execute(null);

        Assert.Empty(fired);

        bool terminalTopmost = !vm.TerminalTopmost;
        vm.TerminalTopmost = terminalTopmost;
        vm.ApplyCommand.Execute(null);

        Assert.Equal([("Terminal", terminalTopmost)], fired);

        vm.ApplyCommand.Execute(null);

        Assert.Single(fired);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ScopeAlwaysOnTop_AppliesToTheExtraScopeWindowsToo()
    {
        var preferences = new UserPreferences();
        preferences.SetWindowGeometry(ViewInstanceOrdinals.ScopeKey(2), new SavedWindowGeometry());
        var vm = new SettingsViewModel(preferences);
        bool topmost = !vm.ScopeTopmost;

        vm.ScopeTopmost = topmost;
        vm.ApplyCommand.Execute(null);

        Assert.Equal(topmost, preferences.GetWindowGeometry(MainViewModel.ScopeViewKey)?.IsTopmost);
        Assert.Equal(topmost, preferences.GetWindowGeometry("ScopeView#2")?.IsTopmost);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Apply_WritesEverySoundCueSetting()
    {
        var picker = new FakeFilePickerService();
        picker.QueueOpenFile(@"C:\sounds\mine.wav");
        var vm = new SettingsViewModel { FilePicker = picker, SoundCueSayEnabled = false };
        vm.SelectedSoundCueSayIndex = vm.SoundCueSayChoices.Count - 1;
        vm.SoundCueWarningEnabled = false;
        vm.SelectedSoundCueWarningIndex = 2;
        vm.SoundCueVolume = 25;
        vm.ApplyCommand.Execute(null);

        var saved = new UserPreferences();
        Assert.False(saved.SoundCueSayEnabled);
        Assert.Equal(SoundCueCatalog.OwnFileId, saved.SoundCueSaySound);
        Assert.Equal(@"C:\sounds\mine.wav", saved.SoundCueSayFile);
        Assert.False(saved.SoundCueWarningEnabled);
        Assert.Equal("wrn-glass-ding", saved.SoundCueWarningSound);
        Assert.Equal(25, saved.SoundCueVolume);
        RecordedCall call = Assert.Single(picker.Calls);
        OpenFileOptions options = Assert.IsType<OpenFileOptions>(call.Options);
        Assert.Contains(options.Filters, f => f.Patterns.Contains("*.wav"));
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ChoosingOwnFile_WithAPickedFile_NamesTheFileInTheList()
    {
        var picker = new FakeFilePickerService();
        picker.QueueOpenFile(Path.Combine(Path.GetTempPath(), "sounds", "mine.wav"));
        var vm = new SettingsViewModel { FilePicker = picker };

        vm.SelectedSoundCueWarningIndex = vm.SoundCueWarningChoices.Count - 1;

        Assert.Equal(vm.SoundCueWarningChoices.Count - 1, vm.SelectedSoundCueWarningIndex);
        Assert.Equal("Own file: mine.wav", vm.SoundCueWarningChoices[^1].Label);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ChoosingOwnFile_AndCancellingThePick_RevertsToThePreviousChoice()
    {
        var picker = new FakeFilePickerService();
        picker.QueueOpenFile(null);
        var vm = new SettingsViewModel(UserPreferences.CreateDefaults()) { FilePicker = picker, SelectedSoundCueSayIndex = 1 };

        vm.SelectedSoundCueSayIndex = vm.SoundCueSayChoices.Count - 1;

        Assert.Equal(1, vm.SelectedSoundCueSayIndex);
        Assert.Null(vm.SoundCueSayFile);
        Assert.Equal(SettingsViewModel.OwnSoundFileLabel, vm.SoundCueSayChoices[^1].Label);
        Assert.Single(picker.Calls);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ChoosingOwnFile_WhenThePickerThrows_RevertsToThePreviousChoice()
    {
        var vm = new SettingsViewModel(UserPreferences.CreateDefaults()) { FilePicker = new ThrowingFilePicker(), SelectedSoundCueSayIndex = 1 };

        Exception? thrown = Record.Exception(() => vm.SelectedSoundCueSayIndex = vm.SoundCueSayChoices.Count - 1);

        Assert.Null(thrown);
        Assert.Equal(1, vm.SelectedSoundCueSayIndex);
        Assert.Null(vm.SoundCueSayFile);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void ChooseFile_WithAnOwnFileSelected_PicksAnotherAndApplySavesIt()
    {
        string first = Path.Combine(Path.GetTempPath(), "sounds", "a.wav");
        string second = Path.Combine(Path.GetTempPath(), "sounds", "b.wav");
        var picker = new FakeFilePickerService();
        picker.QueueOpenFile(first);
        picker.QueueOpenFile(second);
        var vm = new SettingsViewModel { FilePicker = picker };
        vm.SelectedSoundCueSayIndex = vm.SoundCueSayChoices.Count - 1;
        Assert.Equal("Own file: a.wav", vm.SoundCueSayChoices[^1].Label);

        vm.ChooseSoundCueSayFileCommand.Execute(null);
        vm.ApplyCommand.Execute(null);

        Assert.Equal("Own file: b.wav", vm.SoundCueSayChoices[^1].Label);
        Assert.Equal(vm.SoundCueSayChoices.Count - 1, vm.SelectedSoundCueSayIndex);
        var saved = new UserPreferences();
        Assert.Equal(SoundCueCatalog.OwnFileId, saved.SoundCueSaySound);
        Assert.Equal(second, saved.SoundCueSayFile);
    }

    private sealed class ThrowingFilePicker : IFilePickerService
    {
        public Task<string?> OpenFileAsync(OpenFileOptions options) => throw new InvalidOperationException("The picker failed");

        public Task<IReadOnlyList<string>> OpenFilesAsync(OpenFileOptions options) => throw new InvalidOperationException("The picker failed");

        public Task<string?> SaveFileAsync(SaveFileOptions options) => throw new InvalidOperationException("The picker failed");

        public Task<string?> OpenFolderAsync(OpenFolderOptions options) => throw new InvalidOperationException("The picker failed");
    }
}
